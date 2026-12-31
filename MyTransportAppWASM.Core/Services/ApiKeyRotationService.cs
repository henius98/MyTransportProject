using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MyTransportAppWASM.Core.Services;

public sealed class ApiKeyRotationService : IApiKeyRotationService, IDisposable
{
  public static readonly TimeSpan QuotaCooldownDuration = TimeSpan.FromMinutes(15);

  internal const string BootFailoverSessionKey = "gmaps-boot-failover:v1";
  internal const string MapRouteStashSessionKey = "map-reload-route-stash:v1";

  private readonly IConfiguration _configuration;
  private readonly IUserSettingsService _userSettings;
  private readonly IAuthSessionService? _authSession;
  private readonly IJSRuntime? _jsRuntime;
  private readonly UserSettingsOptions _options;
  private readonly ILogger<ApiKeyRotationService> _logger;
  private readonly Func<DateTimeOffset> _utcNow;

  private readonly SemaphoreSlim _gate = new(1, 1);
  private readonly Dictionary<ApiKeyProvider, DefaultKeyFailure> _defaultFailures = new();
  private int _disposed;

  public event Action<ApiKeyProvider?>? KeysChanged;

  public string? LoadedGoogleMapsKey { get; private set; }

  private sealed record DefaultKeyFailure(ApiKeyFailureKind Kind, long? CooldownUntilUnixSeconds);

  public ApiKeyRotationService(
    IConfiguration configuration,
    IUserSettingsService userSettings,
    IJSRuntime? jsRuntime = null,
    IOptions<UserSettingsOptions>? userSettingsOptions = null,
    ILogger<ApiKeyRotationService>? logger = null,
    Func<DateTimeOffset>? utcNow = null,
    IAuthSessionService? authSession = null)
  {
    _configuration = configuration;
    _userSettings = userSettings;
    _authSession = authSession;
    _jsRuntime = jsRuntime;
    _options = userSettingsOptions?.Value ?? UserSettingsOptions.Default;
    _logger = logger ?? NullLogger<ApiKeyRotationService>.Instance;
    _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    _userSettings.SettingsChanged += HandleSettingsChanged;
    if (_authSession is not null)
    {
      _authSession.StateChanged += HandleAuthStateChanged;
    }
  }

  public void RecordGoogleMapsBootstrapped(string? apiKey)
  {
    var normalized = AppOptionsBinder.NormalizeConfiguredApiKey(apiKey);
    if (!string.IsNullOrEmpty(normalized) && string.IsNullOrEmpty(LoadedGoogleMapsKey))
    {
      LoadedGoogleMapsKey = normalized;
    }
  }

  public bool RequiresGoogleMapsReload(string? activeKey)
  {
    if (string.IsNullOrEmpty(LoadedGoogleMapsKey)) return false;
    var normalizedActive = AppOptionsBinder.NormalizeConfiguredApiKey(activeKey);
    return !string.Equals(LoadedGoogleMapsKey, normalizedActive, StringComparison.Ordinal);
  }

  public async ValueTask<string> GetActiveKeyAsync(ApiKeyProvider provider, CancellationToken cancellationToken = default)
  {
    var settings = await ReadApiKeysAsync();
    var resolved = ResolveProvider(provider, settings, _utcNow().ToUnixTimeSeconds());
    return resolved.ActiveKey;
  }

  public async ValueTask<IReadOnlyList<string>> GetOrderedCandidatesAsync(
    ApiKeyProvider provider,
    CancellationToken cancellationToken = default)
  {
    var settings = await ReadApiKeysAsync();
    var nowUnix = _utcNow().ToUnixTimeSeconds();
    var resolved = ResolveProvider(provider, settings, nowUnix);
    var entries = settings.GetProvider(provider)?.Entries ?? [];

    var candidates = new List<string>(entries.Count + 1);
    var seen = new HashSet<string>(StringComparer.Ordinal);

    void AddUnique(string candidate)
    {
      if (seen.Add(candidate))
      {
        candidates.Add(candidate);
      }
    }

    var defaultKey = GetConfiguredDefaultKey(provider);
    var supportsPublic = SupportsPublicFallback(provider);
    var hasDefaultFallback = !string.IsNullOrEmpty(defaultKey) || supportsPublic;

    if (resolved.IsUsingDefaultFallback)
    {
      if (hasDefaultFallback && !IsDefaultOnCooldown(provider, nowUnix))
      {
        AddUnique(defaultKey);
      }

      // Append any healthy enabled user keys so a failing default can recover back to user keys.
      foreach (var entry in entries)
      {
        if (IsHealthy(entry, nowUnix))
        {
          AddUnique(entry.Key);
        }
      }

      if (candidates.Count == 0 && hasDefaultFallback)
      {
        AddUnique(defaultKey);
      }

      return candidates;
    }

    var startIndex = resolved.ActiveEntryIndex >= 0 ? resolved.ActiveEntryIndex : 0;
    for (var offset = 0; offset < entries.Count; offset++)
    {
      var entry = entries[(startIndex + offset) % entries.Count];
      if (IsHealthy(entry, nowUnix))
      {
        AddUnique(entry.Key);
      }
    }

    if (hasDefaultFallback)
    {
      AddUnique(defaultKey);
    }

    return candidates;
  }

  public async ValueTask<ApiKeyProviderSnapshot> GetProviderSnapshotAsync(
    ApiKeyProvider provider,
    CancellationToken cancellationToken = default)
  {
    var settings = await ReadApiKeysAsync();
    var nowUnix = _utcNow().ToUnixTimeSeconds();
    var resolved = ResolveProvider(provider, settings, nowUnix);
    var entries = settings.GetProvider(provider)?.Entries ?? [];
    var defaultKey = GetConfiguredDefaultKey(provider);

    var views = new List<ApiKeyEntryView>(entries.Count);
    for (var i = 0; i < entries.Count; i++)
    {
      var entry = entries[i];
      var status = GetEntryStatus(entry, isActive: !resolved.IsUsingDefaultFallback && i == resolved.ActiveEntryIndex, nowUnix);
      views.Add(new ApiKeyEntryView(
        Id: entry.Id,
        Label: entry.Label ?? string.Empty,
        Key: entry.Key,
        MaskedKey: UserApiKeyEntry.MaskKey(entry.Key),
        Enabled: entry.Enabled,
        Status: status,
        CooldownUntilUnixSeconds: entry.CooldownUntil is > 0 && entry.CooldownUntil > nowUnix ? entry.CooldownUntil : null));
    }

    return new ApiKeyProviderSnapshot(
      Provider: provider,
      Entries: views,
      HasDefaultKey: !string.IsNullOrEmpty(defaultKey),
      SupportsPublicFallback: SupportsPublicFallback(provider),
      IsUsingDefaultFallback: resolved.IsUsingDefaultFallback,
      IsDefaultOnCooldown: IsDefaultOnCooldown(provider, nowUnix),
      ActiveKey: resolved.ActiveKey,
      ActiveEntryId: resolved.ActiveEntryId,
      MaxEntries: _options.MaxApiKeysPerProvider);
  }

  public async ValueTask<bool> ReportFailureAsync(
    ApiKeyProvider provider,
    string? failedKey,
    ApiKeyFailureKind failureKind,
    CancellationToken cancellationToken = default)
  {
    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    var normalizedFailedKey = AppOptionsBinder.NormalizeConfiguredApiKey(failedKey);
    var nowUnix = _utcNow().ToUnixTimeSeconds();

    await _gate.WaitAsync(cancellationToken);
    try
    {
      var settings = await ReadApiKeysAsync();
      var providerSettings = CloneProviderOrNew(settings.GetProvider(provider));
      var entries = providerSettings.Entries ??= [];
      var failedIndex = !string.IsNullOrEmpty(normalizedFailedKey)
        ? entries.FindIndex(e => string.Equals(e.Key, normalizedFailedKey, StringComparison.Ordinal))
        : -1;

      if (failedIndex >= 0)
      {
        var entry = entries[failedIndex];
        var alreadyUnhealthy = failureKind == ApiKeyFailureKind.AuthQuarantine
          ? entry.AuthFailed
          : entry.AuthFailed || (entry.CooldownUntil is { } until && until > nowUnix);

        if (alreadyUnhealthy)
        {
          // Avoid duplicate Firestore writes when parallel requests fail on the same key.
          var remainingHealthy = FindNextHealthyUserIndex(entries, (failedIndex + 1) % entries.Count, nowUnix);
          if (remainingHealthy >= 0) return true;
          var fallback = GetConfiguredDefaultKey(provider);
          return (!string.IsNullOrEmpty(fallback) || SupportsPublicFallback(provider))
            && !IsDefaultOnCooldown(provider, nowUnix);
        }

        var resolvedBefore = ResolveProvider(provider, settings, nowUnix);
        entries[failedIndex] = failureKind == ApiKeyFailureKind.AuthQuarantine
          ? entry with { AuthFailed = true, CooldownUntil = null }
          : entry with { CooldownUntil = nowUnix + (long)QuotaCooldownDuration.TotalSeconds };

        var nextIndex = FindNextHealthyUserIndex(entries, (failedIndex + 1) % entries.Count, nowUnix);

        // Only advance ActiveKeyId when the failing key was the currently active entry.
        if (!resolvedBefore.IsUsingDefaultFallback
            && string.Equals(resolvedBefore.ActiveEntryId, entry.Id, StringComparison.Ordinal))
        {
          providerSettings.ActiveKeyId = nextIndex >= 0
            ? entries[nextIndex].Id
            : ApiKeyProviderSettings.DefaultFallbackId;
        }

        await SaveProviderLockedAsync(settings, provider, providerSettings);

        if (nextIndex >= 0)
        {
          return true;
        }

        var defaultKey = GetConfiguredDefaultKey(provider);
        return (!string.IsNullOrEmpty(defaultKey) || SupportsPublicFallback(provider))
          && !IsDefaultOnCooldown(provider, nowUnix);
      }

      // Failed key is the appsettings default key (or anonymous public fallback).
      var defaultFallback = GetConfiguredDefaultKey(provider);
      if (string.Equals(normalizedFailedKey, defaultFallback, StringComparison.Ordinal))
      {
        _defaultFailures[provider] = failureKind == ApiKeyFailureKind.AuthQuarantine
          ? new DefaultKeyFailure(failureKind, null)
          : new DefaultKeyFailure(failureKind, nowUnix + (long)QuotaCooldownDuration.TotalSeconds);

        var recoveredIndex = FindNextHealthyUserIndex(entries, 0, nowUnix);
        if (recoveredIndex >= 0)
        {
          providerSettings.ActiveKeyId = entries[recoveredIndex].Id;
          await SaveProviderLockedAsync(settings, provider, providerSettings);
          return true;
        }

        KeysChanged?.Invoke(provider);
        return false;
      }

      return false;
    }
    finally
    {
      ReleaseGateSafely();
    }
  }

  public async Task<string?> AddKeyAsync(
    ApiKeyProvider provider,
    string? label,
    string key,
    CancellationToken cancellationToken = default)
  {
    var normalizedKey = UserApiKeyEntry.NormalizeKey(key);
    if (normalizedKey is null)
    {
      return "ApiKeyValidationInvalid";
    }

    await _gate.WaitAsync(cancellationToken);
    try
    {
      var settings = await ReadApiKeysAsync();
      var providerSettings = CloneProviderOrNew(settings.GetProvider(provider));
      var entries = providerSettings.Entries ??= [];

      if (entries.Count >= _options.MaxApiKeysPerProvider)
      {
        return "ApiKeyValidationMaxReached";
      }

      if (entries.Any(e => string.Equals(e.Key, normalizedKey, StringComparison.Ordinal)))
      {
        return "ApiKeyValidationDuplicate";
      }

      var existingIds = new HashSet<string>(entries.Select(e => e.Id), StringComparer.Ordinal);
      var newId = UserApiKeyEntry.CreateUniqueId(existingIds);
      entries.Add(new UserApiKeyEntry
      {
        Id = newId,
        Label = UserSettings.NormalizeText(label, UserApiKeyEntry.MaxLabelLength),
        Key = normalizedKey,
        Enabled = true,
        AuthFailed = false,
        CooldownUntil = null
      });

      // Activate the new user key when currently on appsettings default or unset.
      if (string.IsNullOrEmpty(providerSettings.ActiveKeyId)
          || string.Equals(providerSettings.ActiveKeyId, ApiKeyProviderSettings.DefaultFallbackId, StringComparison.Ordinal))
      {
        providerSettings.ActiveKeyId = newId;
      }

      await SaveProviderLockedAsync(settings, provider, providerSettings);
      return null;
    }
    finally
    {
      ReleaseGateSafely();
    }
  }

  public async Task<string?> UpdateKeyAsync(
    ApiKeyProvider provider,
    string entryId,
    string? label,
    string key,
    CancellationToken cancellationToken = default)
  {
    var normalizedKey = UserApiKeyEntry.NormalizeKey(key);
    if (normalizedKey is null)
    {
      return "ApiKeyValidationInvalid";
    }

    await _gate.WaitAsync(cancellationToken);
    try
    {
      var settings = await ReadApiKeysAsync();
      var providerSettings = CloneProviderOrNew(settings.GetProvider(provider));
      var entries = providerSettings.Entries ??= [];
      var index = entries.FindIndex(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
      if (index < 0) return null;

      if (entries.Where((_, i) => i != index).Any(e => string.Equals(e.Key, normalizedKey, StringComparison.Ordinal)))
      {
        return "ApiKeyValidationDuplicate";
      }

      var existing = entries[index];
      var keyChanged = !string.Equals(existing.Key, normalizedKey, StringComparison.Ordinal);
      entries[index] = existing with
      {
        Label = UserSettings.NormalizeText(label, UserApiKeyEntry.MaxLabelLength),
        Key = normalizedKey,
        AuthFailed = keyChanged ? false : existing.AuthFailed,
        CooldownUntil = keyChanged ? null : existing.CooldownUntil
      };

      if (keyChanged
          && existing.Enabled
          && string.Equals(providerSettings.ActiveKeyId, ApiKeyProviderSettings.DefaultFallbackId, StringComparison.Ordinal))
      {
        providerSettings.ActiveKeyId = existing.Id;
      }

      await SaveProviderLockedAsync(settings, provider, providerSettings);
      return null;
    }
    finally
    {
      ReleaseGateSafely();
    }
  }

  public async Task SetKeyEnabledAsync(
    ApiKeyProvider provider,
    string entryId,
    bool enabled,
    CancellationToken cancellationToken = default)
  {
    var nowUnix = _utcNow().ToUnixTimeSeconds();
    await _gate.WaitAsync(cancellationToken);
    try
    {
      var settings = await ReadApiKeysAsync();
      var providerSettings = CloneProviderOrNew(settings.GetProvider(provider));
      var entries = providerSettings.Entries ??= [];
      var index = entries.FindIndex(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
      if (index < 0) return;

      entries[index] = entries[index] with { Enabled = enabled };

      if (!enabled && string.Equals(providerSettings.ActiveKeyId, entryId, StringComparison.Ordinal))
      {
        var nextIndex = FindNextHealthyUserIndex(entries, (index + 1) % entries.Count, nowUnix);
        providerSettings.ActiveKeyId = nextIndex >= 0
          ? entries[nextIndex].Id
          : ApiKeyProviderSettings.DefaultFallbackId;
      }
      else if (enabled
               && IsHealthy(entries[index], nowUnix)
               && (string.IsNullOrEmpty(providerSettings.ActiveKeyId)
                   || string.Equals(providerSettings.ActiveKeyId, ApiKeyProviderSettings.DefaultFallbackId, StringComparison.Ordinal)))
      {
        providerSettings.ActiveKeyId = entries[index].Id;
      }

      await SaveProviderLockedAsync(settings, provider, providerSettings);
    }
    finally
    {
      ReleaseGateSafely();
    }
  }

  public async Task MoveKeyAsync(
    ApiKeyProvider provider,
    string entryId,
    int delta,
    CancellationToken cancellationToken = default)
  {
    if (delta == 0) return;
    await _gate.WaitAsync(cancellationToken);
    try
    {
      var settings = await ReadApiKeysAsync();
      var providerSettings = CloneProviderOrNew(settings.GetProvider(provider));
      var entries = providerSettings.Entries ??= [];
      var index = entries.FindIndex(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
      var targetIndex = index + delta;
      if (index < 0 || targetIndex < 0 || targetIndex >= entries.Count) return;

      (entries[index], entries[targetIndex]) = (entries[targetIndex], entries[index]);
      await SaveProviderLockedAsync(settings, provider, providerSettings);
    }
    finally
    {
      ReleaseGateSafely();
    }
  }

  public async Task RemoveKeyAsync(
    ApiKeyProvider provider,
    string entryId,
    CancellationToken cancellationToken = default)
  {
    var nowUnix = _utcNow().ToUnixTimeSeconds();
    await _gate.WaitAsync(cancellationToken);
    try
    {
      var settings = await ReadApiKeysAsync();
      var providerSettings = CloneProviderOrNew(settings.GetProvider(provider));
      var entries = providerSettings.Entries ??= [];
      var index = entries.FindIndex(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
      if (index < 0) return;

      entries.RemoveAt(index);

      if (string.Equals(providerSettings.ActiveKeyId, entryId, StringComparison.Ordinal))
      {
        if (entries.Count == 0)
        {
          providerSettings.ActiveKeyId = null;
        }
        else
        {
          var nextIndex = FindNextHealthyUserIndex(entries, index % entries.Count, nowUnix);
          providerSettings.ActiveKeyId = nextIndex >= 0
            ? entries[nextIndex].Id
            : ApiKeyProviderSettings.DefaultFallbackId;
        }
      }

      await SaveProviderLockedAsync(settings, provider, entries.Count == 0 ? null : providerSettings);
    }
    finally
    {
      ReleaseGateSafely();
    }
  }

  public async Task RotateNextAsync(ApiKeyProvider provider, CancellationToken cancellationToken = default)
  {
    var nowUnix = _utcNow().ToUnixTimeSeconds();
    await _gate.WaitAsync(cancellationToken);
    try
    {
      var settings = await ReadApiKeysAsync();
      var providerSettings = CloneProviderOrNew(settings.GetProvider(provider));
      var entries = providerSettings.Entries ??= [];
      if (entries.Count == 0) return;

      var resolved = ResolveProvider(provider, settings, nowUnix);
      if (resolved.IsUsingDefaultFallback)
      {
        var firstHealthy = FindNextHealthyUserIndex(entries, 0, nowUnix);
        if (firstHealthy >= 0)
        {
          providerSettings.ActiveKeyId = entries[firstHealthy].Id;
          await SaveProviderLockedAsync(settings, provider, providerSettings);
        }
        return;
      }

      // Advance circularly among healthy enabled user keys; if only 1 healthy user key exists, rotate to default fallback.
      var nextIndex = FindNextHealthyUserIndex(entries, (resolved.ActiveEntryIndex + 1) % entries.Count, nowUnix);
      if (nextIndex >= 0 && nextIndex != resolved.ActiveEntryIndex)
      {
        providerSettings.ActiveKeyId = entries[nextIndex].Id;
      }
      else
      {
        providerSettings.ActiveKeyId = ApiKeyProviderSettings.DefaultFallbackId;
      }

      await SaveProviderLockedAsync(settings, provider, providerSettings);
    }
    finally
    {
      ReleaseGateSafely();
    }
  }

  public async Task ResetKeyStatusAsync(
    ApiKeyProvider provider,
    string? entryId = null,
    CancellationToken cancellationToken = default)
  {
    await _gate.WaitAsync(cancellationToken);
    try
    {
      if (entryId is null)
      {
        _defaultFailures.Remove(provider);
      }

      var settings = await ReadApiKeysAsync();
      var providerSettings = CloneProviderOrNew(settings.GetProvider(provider));
      var entries = providerSettings.Entries ??= [];
      var changed = false;

      for (var i = 0; i < entries.Count; i++)
      {
        if (entryId is not null && !string.Equals(entries[i].Id, entryId, StringComparison.Ordinal))
        {
          continue;
        }

        if (entries[i].AuthFailed || entries[i].CooldownUntil is not null)
        {
          entries[i] = entries[i] with { AuthFailed = false, CooldownUntil = null };
          changed = true;
        }
      }

      if (string.Equals(providerSettings.ActiveKeyId, ApiKeyProviderSettings.DefaultFallbackId, StringComparison.Ordinal))
      {
        var firstEnabled = entries.FindIndex(e => e.Enabled && !e.AuthFailed);
        if (firstEnabled >= 0)
        {
          providerSettings.ActiveKeyId = entries[firstEnabled].Id;
          changed = true;
        }
      }

      if (changed)
      {
        await SaveProviderLockedAsync(settings, provider, providerSettings);
      }
      else
      {
        KeysChanged?.Invoke(provider);
      }
    }
    finally
    {
      ReleaseGateSafely();
    }
  }

  public async ValueTask<bool> TryConsumeBootAutoReloadSlotAsync(
    string? failedKey,
    string? nextKey,
    CancellationToken cancellationToken = default)
  {
    if (_jsRuntime is null) return false;
    var normFailed = AppOptionsBinder.NormalizeConfiguredApiKey(failedKey);
    var normNext = AppOptionsBinder.NormalizeConfiguredApiKey(nextKey);
    if (string.IsNullOrEmpty(normFailed) && string.IsNullOrEmpty(normNext)) return false;

    // Store non-reversible short hashes so raw keys never touch shared sessionStorage.
    var pairToken = $"{HashKeyToken(normFailed)}->{HashKeyToken(normNext)}";

    try
    {
      var existing = await _jsRuntime.InvokeAsync<string?>("sessionStorage.getItem", cancellationToken, BootFailoverSessionKey);
      var seen = string.IsNullOrEmpty(existing)
        ? new List<string>()
        : JsonSerializer.Deserialize(existing, AppJsonSerializerContext.Default.ListString) ?? new List<string>();

      if (seen.Contains(pairToken, StringComparer.Ordinal) || seen.Count >= _options.MaxApiKeysPerProvider + 1)
      {
        return false;
      }

      seen.Add(pairToken);
      await _jsRuntime.InvokeVoidAsync(
        "sessionStorage.setItem",
        cancellationToken,
        BootFailoverSessionKey,
        JsonSerializer.Serialize(seen, AppJsonSerializerContext.Default.ListString));
      return true;
    }
    catch (Exception ex) when (ex is JSException or InvalidOperationException or OperationCanceledException or JsonException)
    {
      return false;
    }
  }

  public async ValueTask StashMapRouteInputsAsync(MapRouteReloadStash stash, CancellationToken cancellationToken = default)
  {
    if (_jsRuntime is null) return;
    try
    {
      var json = JsonSerializer.Serialize(stash, AppJsonSerializerContext.Default.MapRouteReloadStash);
      await _jsRuntime.InvokeVoidAsync("sessionStorage.setItem", cancellationToken, MapRouteStashSessionKey, json);
    }
    catch (Exception ex) when (ex is JSException or InvalidOperationException or OperationCanceledException)
    {
      if (_logger.IsEnabled(LogLevel.Debug))
      {
        _logger.LogDebug("Could not stash map route inputs before reload: {Message}", ex.Message);
      }
    }
  }

  public async ValueTask<MapRouteReloadStash?> ConsumeMapRouteInputsAsync(CancellationToken cancellationToken = default)
  {
    if (_jsRuntime is null) return null;
    try
    {
      var json = await _jsRuntime.InvokeAsync<string?>("sessionStorage.getItem", cancellationToken, MapRouteStashSessionKey);
      if (string.IsNullOrWhiteSpace(json)) return null;

      await _jsRuntime.InvokeVoidAsync("sessionStorage.removeItem", cancellationToken, MapRouteStashSessionKey);
      return JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.MapRouteReloadStash);
    }
    catch (Exception ex) when (ex is JSException or InvalidOperationException or OperationCanceledException or JsonException)
    {
      return null;
    }
  }

  private async Task<ApiKeyRotationSettings> ReadApiKeysAsync()
  {
    var userSettings = await _userSettings.GetSettingsAsync();
    return ApiKeyRotationSettings.Normalize(userSettings.ApiKeys, _options.MaxApiKeysPerProvider);
  }

  private async Task SaveProviderLockedAsync(
    ApiKeyRotationSettings current,
    ApiKeyProvider provider,
    ApiKeyProviderSettings? providerSettings)
  {
    var updated = ApiKeyRotationSettings.Normalize(
      current.WithProvider(provider, providerSettings),
      _options.MaxApiKeysPerProvider);
    await _userSettings.UpdateApiKeysAsync(updated);
    KeysChanged?.Invoke(provider);
  }

  private void HandleSettingsChanged(UserSettings settings)
  {
    if (Volatile.Read(ref _disposed) != 0) return;
    KeysChanged?.Invoke(null);
  }

  private void HandleAuthStateChanged(AuthSessionState state)
  {
    if (Volatile.Read(ref _disposed) != 0) return;
    _defaultFailures.Clear();
    KeysChanged?.Invoke(null);
  }

  private ResolvedProvider ResolveProvider(ApiKeyProvider provider, ApiKeyRotationSettings settings, long nowUnix)
  {
    var providerSettings = settings.GetProvider(provider);
    var entries = providerSettings?.Entries ?? [];
    var defaultKey = GetConfiguredDefaultKey(provider);

    if (entries.Count == 0)
    {
      return new ResolvedProvider(-1, ApiKeyProviderSettings.DefaultFallbackId, defaultKey, true);
    }

    var activeId = providerSettings?.ActiveKeyId;
    if (string.Equals(activeId, ApiKeyProviderSettings.DefaultFallbackId, StringComparison.Ordinal))
    {
      // Stay sticky on appsettings default unless default itself failed and a user key recovered.
      if (!IsDefaultOnCooldown(provider, nowUnix))
      {
        return new ResolvedProvider(-1, ApiKeyProviderSettings.DefaultFallbackId, defaultKey, true);
      }

      var recovered = FindNextHealthyUserIndex(entries, 0, nowUnix);
      if (recovered >= 0)
      {
        return new ResolvedProvider(recovered, entries[recovered].Id, entries[recovered].Key, false);
      }

      return new ResolvedProvider(-1, ApiKeyProviderSettings.DefaultFallbackId, defaultKey, true);
    }

    var activeIndex = !string.IsNullOrEmpty(activeId)
      ? entries.FindIndex(e => string.Equals(e.Id, activeId, StringComparison.Ordinal))
      : -1;

    if (activeIndex >= 0 && IsHealthy(entries[activeIndex], nowUnix))
    {
      return new ResolvedProvider(activeIndex, entries[activeIndex].Id, entries[activeIndex].Key, false);
    }

    var start = activeIndex >= 0 ? (activeIndex + 1) % entries.Count : 0;
    var nextHealthy = FindNextHealthyUserIndex(entries, start, nowUnix);
    if (nextHealthy >= 0)
    {
      return new ResolvedProvider(nextHealthy, entries[nextHealthy].Id, entries[nextHealthy].Key, false);
    }

    return new ResolvedProvider(-1, ApiKeyProviderSettings.DefaultFallbackId, defaultKey, true);
  }

  private string GetConfiguredDefaultKey(ApiKeyProvider provider) => provider switch
  {
    ApiKeyProvider.GoogleMaps => AppOptionsBinder.NormalizeConfiguredApiKey(_configuration["GoogleMaps:ApiKey"]),
    ApiKeyProvider.OpenWeatherMap => AppOptionsBinder.NormalizeConfiguredApiKey(_configuration["OpenWeatherMap:ApiKey"]),
    ApiKeyProvider.MetMalaysia => AppOptionsBinder.NormalizeConfiguredApiKey(_configuration["WeatherProviders:MetMalaysia:ApiKey"]),
    ApiKeyProvider.SingaporeNea => AppOptionsBinder.NormalizeConfiguredApiKey(_configuration["WeatherProviders:SingaporeNEA:ApiKey"]),
    _ => string.Empty
  };

  private static bool SupportsPublicFallback(ApiKeyProvider provider) =>
    provider is ApiKeyProvider.MetMalaysia or ApiKeyProvider.SingaporeNea;

  private bool IsDefaultOnCooldown(ApiKeyProvider provider, long nowUnix)
  {
    if (!_defaultFailures.TryGetValue(provider, out var failure)) return false;
    if (failure.Kind == ApiKeyFailureKind.AuthQuarantine) return true;
    if (failure.CooldownUntilUnixSeconds is { } until && until > nowUnix) return true;
    _defaultFailures.Remove(provider);
    return false;
  }

  private static bool IsHealthy(UserApiKeyEntry entry, long nowUnix) =>
    entry.Enabled
    && !entry.AuthFailed
    && (entry.CooldownUntil is null || entry.CooldownUntil <= nowUnix);

  private static ApiKeyEntryStatus GetEntryStatus(UserApiKeyEntry entry, bool isActive, long nowUnix)
  {
    if (!entry.Enabled) return ApiKeyEntryStatus.Disabled;
    if (entry.AuthFailed) return ApiKeyEntryStatus.AuthFailed;
    if (entry.CooldownUntil is > 0 && entry.CooldownUntil > nowUnix) return ApiKeyEntryStatus.Cooldown;
    return isActive ? ApiKeyEntryStatus.Active : ApiKeyEntryStatus.Standby;
  }

  private static int FindNextHealthyUserIndex(List<UserApiKeyEntry> entries, int startIndex, long nowUnix)
  {
    if (entries.Count == 0) return -1;
    for (var offset = 0; offset < entries.Count; offset++)
    {
      var index = (startIndex + offset) % entries.Count;
      if (IsHealthy(entries[index], nowUnix))
      {
        return index;
      }
    }
    return -1;
  }

  private static string HashKeyToken(string key)
  {
    if (string.IsNullOrEmpty(key)) return "empty";
    var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
    return Convert.ToHexString(hash.AsSpan(0, 4));
  }

  private static ApiKeyProviderSettings CloneProviderOrNew(ApiKeyProviderSettings? provider) =>
    provider is null
      ? new ApiKeyProviderSettings { Entries = [] }
      : new ApiKeyProviderSettings
      {
        ActiveKeyId = provider.ActiveKeyId,
        Entries = provider.Entries?.Select(e => e with { }).ToList() ?? []
      };

  private void ReleaseGateSafely()
  {
    if (Volatile.Read(ref _disposed) != 0) return;
    try
    {
      _gate.Release();
    }
    catch (ObjectDisposedException)
    {
    }
  }

  public void Dispose()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
    _userSettings.SettingsChanged -= HandleSettingsChanged;
    if (_authSession is not null)
    {
      _authSession.StateChanged -= HandleAuthStateChanged;
    }
    _gate.Dispose();
  }

  private readonly record struct ResolvedProvider(
    int ActiveEntryIndex,
    string ActiveEntryId,
    string ActiveKey,
    bool IsUsingDefaultFallback);
}
