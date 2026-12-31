using Microsoft.Extensions.Configuration;
using Microsoft.JSInterop;
using Moq;

namespace MyTransportAppWASM.Tests;

public class ApiKeyRotationServiceTests
{
  [Fact]
  public async Task StickyRotation_StaysOnKey2AfterKey1CooldownExpires_AndWrapsToRecoveredKey1BeforeDefault()
  {
    var clock = new FakeClock(new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));
    var settings = new FakeUserSettingsService();
    using var service = CreateService(settings, clock, defaultGoogleMaps: "default-gm-key");

    Assert.Null(await service.AddKeyAsync(ApiKeyProvider.GoogleMaps, "Key A", "user-key-1111"));
    Assert.Null(await service.AddKeyAsync(ApiKeyProvider.GoogleMaps, "Key B", "user-key-2222"));

    Assert.Equal("user-key-1111", await service.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps));

    // Key 1 hits 429 quota -> 15-minute cooldown, advances to Key 2.
    var hasNext = await service.ReportFailureAsync(ApiKeyProvider.GoogleMaps, "user-key-1111", ApiKeyFailureKind.QuotaCooldown);
    Assert.True(hasNext);
    Assert.Equal("user-key-2222", await service.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps));

    // 20 minutes pass (Key 1 cooldown expired) -> stays sticky on Key 2!
    clock.Advance(TimeSpan.FromMinutes(20));
    Assert.Equal("user-key-2222", await service.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps));

    // Key 2 later hits 429 -> wraps around to recovered Key 1 BEFORE touching appsettings default!
    hasNext = await service.ReportFailureAsync(ApiKeyProvider.GoogleMaps, "user-key-2222", ApiKeyFailureKind.QuotaCooldown);
    Assert.True(hasNext);
    Assert.Equal("user-key-1111", await service.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps));

    // Key 1 also hits 429 while Key 2 is still on cooldown -> falls back to appsettings default.
    hasNext = await service.ReportFailureAsync(ApiKeyProvider.GoogleMaps, "user-key-1111", ApiKeyFailureKind.QuotaCooldown);
    Assert.True(hasNext);
    Assert.Equal("default-gm-key", await service.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps));
  }

  [Fact]
  public async Task AuthQuarantine_PersistsPastCooldownWindow_UntilEditedOrReset()
  {
    var clock = new FakeClock(new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));
    var settings = new FakeUserSettingsService();
    using var service = CreateService(settings, clock, defaultOpenWeather: "default-owm-key");

    Assert.Null(await service.AddKeyAsync(ApiKeyProvider.OpenWeatherMap, "Personal", "owm-user-bad-1"));
    var snapshotBefore = await service.GetProviderSnapshotAsync(ApiKeyProvider.OpenWeatherMap);
    var entryId = snapshotBefore.Entries[0].Id;

    var hasNext = await service.ReportFailureAsync(ApiKeyProvider.OpenWeatherMap, "owm-user-bad-1", ApiKeyFailureKind.AuthQuarantine);
    Assert.True(hasNext);
    Assert.Equal("default-owm-key", await service.GetActiveKeyAsync(ApiKeyProvider.OpenWeatherMap));

    // Even 24 hours later, AuthQuarantine stays quarantined.
    clock.Advance(TimeSpan.FromHours(24));
    var snapshotQuarantined = await service.GetProviderSnapshotAsync(ApiKeyProvider.OpenWeatherMap);
    Assert.Equal(ApiKeyEntryStatus.AuthFailed, snapshotQuarantined.Entries[0].Status);
    Assert.Equal("default-owm-key", await service.GetActiveKeyAsync(ApiKeyProvider.OpenWeatherMap));

    // Editing only the label preserves AuthFailed.
    Assert.Null(await service.UpdateKeyAsync(ApiKeyProvider.OpenWeatherMap, entryId, "Renamed", "owm-user-bad-1"));
    var snapshotRenamed = await service.GetProviderSnapshotAsync(ApiKeyProvider.OpenWeatherMap);
    Assert.Equal(ApiKeyEntryStatus.AuthFailed, snapshotRenamed.Entries[0].Status);

    // Replacing the key value clears AuthFailed and reactivates user key priority.
    Assert.Null(await service.UpdateKeyAsync(ApiKeyProvider.OpenWeatherMap, entryId, "Renamed", "owm-user-good-2"));
    var snapshotUpdated = await service.GetProviderSnapshotAsync(ApiKeyProvider.OpenWeatherMap);
    Assert.Equal(ApiKeyEntryStatus.Active, snapshotUpdated.Entries[0].Status);
    Assert.Equal("owm-user-good-2", await service.GetActiveKeyAsync(ApiKeyProvider.OpenWeatherMap));
  }

  [Fact]
  public async Task Validation_EnforcesMaxFiveKeysAndRejectsDuplicatesAndPlaceholders()
  {
    var clock = new FakeClock(DateTimeOffset.UtcNow);
    var settings = new FakeUserSettingsService();
    using var service = CreateService(settings, clock);

    Assert.Equal("ApiKeyValidationInvalid", await service.AddKeyAsync(ApiKeyProvider.MetMalaysia, null, "   "));
    Assert.Equal("ApiKeyValidationInvalid", await service.AddKeyAsync(ApiKeyProvider.MetMalaysia, null, "__GOOGLE_MAPS_API_KEY__"));
    Assert.Equal("ApiKeyValidationInvalid", await service.AddKeyAsync(ApiKeyProvider.MetMalaysia, null, "line1\nline2"));

    for (var i = 1; i <= 5; i++)
    {
      Assert.Null(await service.AddKeyAsync(ApiKeyProvider.MetMalaysia, $"Key {i}", $"valid-key-000{i}"));
    }

    Assert.Equal("ApiKeyValidationMaxReached", await service.AddKeyAsync(ApiKeyProvider.MetMalaysia, "Key 6", "valid-key-0006"));

    // Duplicate detection on a fresh provider.
    Assert.Null(await service.AddKeyAsync(ApiKeyProvider.SingaporeNea, "Primary", "nea-key-123456"));
    Assert.Equal("ApiKeyValidationDuplicate", await service.AddKeyAsync(ApiKeyProvider.SingaporeNea, "Dup", "nea-key-123456"));
  }

  [Fact]
  public async Task GetOrderedCandidates_IncludesPublicAnonymousFallbackForWeatherProviders()
  {
    var clock = new FakeClock(DateTimeOffset.UtcNow);
    var settings = new FakeUserSettingsService();
    using var service = CreateService(settings, clock);

    Assert.Null(await service.AddKeyAsync(ApiKeyProvider.SingaporeNea, "NEA 1", "nea-key-1"));
    Assert.Null(await service.AddKeyAsync(ApiKeyProvider.SingaporeNea, "NEA 2", "nea-key-2"));

    var candidates = await service.GetOrderedCandidatesAsync(ApiKeyProvider.SingaporeNea);
    Assert.Equal(["nea-key-1", "nea-key-2", string.Empty], candidates);
  }

  [Fact]
  public async Task SessionHelpers_GuardBootAutoReloadAndStashRouteInputsOnce()
  {
    var storage = new Dictionary<string, string>(StringComparer.Ordinal);
    var js = new Mock<IJSRuntime>();
    js.Setup(j => j.InvokeAsync<string?>("sessionStorage.getItem", It.IsAny<CancellationToken>(), It.IsAny<object?[]>()))
      .ReturnsAsync((string _, CancellationToken _, object?[] args) =>
        storage.TryGetValue((string)args[0]!, out var val) ? val : null);
    js.Setup(j => j.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>(
        "sessionStorage.setItem", It.IsAny<CancellationToken>(), It.IsAny<object?[]>()))
      .Callback((string _, CancellationToken _, object?[] args) => storage[(string)args[0]!] = (string)args[1]!)
      .Returns(() => ValueTask.FromResult<Microsoft.JSInterop.Infrastructure.IJSVoidResult>(null!));
    js.Setup(j => j.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>(
        "sessionStorage.removeItem", It.IsAny<CancellationToken>(), It.IsAny<object?[]>()))
      .Callback((string _, CancellationToken _, object?[] args) => storage.Remove((string)args[0]!))
      .Returns(() => ValueTask.FromResult<Microsoft.JSInterop.Infrastructure.IJSVoidResult>(null!));

    var clock = new FakeClock(DateTimeOffset.UtcNow);
    var settings = new FakeUserSettingsService();
    using var service = CreateService(settings, clock, jsRuntime: js.Object);

    Assert.True(await service.TryConsumeBootAutoReloadSlotAsync("bad-1", "good-2"));
    Assert.False(await service.TryConsumeBootAutoReloadSlotAsync("bad-1", "good-2"));

    // Verify raw API keys are never stored in plaintext in sessionStorage.
    var savedFailover = storage[ApiKeyRotationService.BootFailoverSessionKey];
    Assert.DoesNotContain("bad-1", savedFailover, StringComparison.Ordinal);
    Assert.DoesNotContain("good-2", savedFailover, StringComparison.Ordinal);

    await service.StashMapRouteInputsAsync(new MapRouteReloadStash
    {
      Origin = "KL Sentral",
      Destination = "KLCC",
      TravelMode = "DRIVING"
    });

    var restored = await service.ConsumeMapRouteInputsAsync();
    Assert.NotNull(restored);
    Assert.Equal("KL Sentral", restored!.Origin);
    Assert.Equal("KLCC", restored.Destination);
    Assert.Equal("DRIVING", restored.TravelMode);
    Assert.Null(await service.ConsumeMapRouteInputsAsync());
  }

  [Fact]
  public async Task AccountSwitch_DoesNotLeakPreviousUsersKeysAndLoadsNewAccountsKeys()
  {
    var clock = new FakeClock(DateTimeOffset.UtcNow);
    var settings = new FakeUserSettingsService();
    var auth = new Mock<IAuthSessionService>();
    using var service = new ApiKeyRotationService(
      new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
      {
        ["GoogleMaps:ApiKey"] = "default-gm"
      }).Build(),
      settings,
      utcNow: () => clock.UtcNow,
      authSession: auth.Object);

    Assert.Null(await service.AddKeyAsync(ApiKeyProvider.GoogleMaps, "Alice Key", "alice-secret-key"));
    Assert.Equal("alice-secret-key", await service.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps));

    // Simulate logout: UserSettingsService switches backing settings to guest (empty) without firing SettingsChanged.
    var changedCount = 0;
    service.KeysChanged += _ => changedCount++;
    settings.ResetBackingSettings(new UserSettings());
    auth.Raise(a => a.StateChanged += null, AuthSessionState.Anonymous);

    Assert.Equal(1, changedCount);
    Assert.Equal("default-gm", await service.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps));
    Assert.Empty((await service.GetProviderSnapshotAsync(ApiKeyProvider.GoogleMaps)).Entries);
  }

  [Fact]
  public async Task ParallelFailuresOnSameKey_DoNotWriteTwiceOrClobberManualRotation()
  {
    var clock = new FakeClock(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));
    var settings = new FakeUserSettingsService();
    using var service = CreateService(settings, clock, defaultGoogleMaps: "default-gm");

    Assert.Null(await service.AddKeyAsync(ApiKeyProvider.SingaporeNea, "K1", "nea-key-1"));
    Assert.Null(await service.AddKeyAsync(ApiKeyProvider.SingaporeNea, "K2", "nea-key-2"));
    Assert.Null(await service.AddKeyAsync(ApiKeyProvider.SingaporeNea, "K3", "nea-key-3"));

    var writesBefore = settings.WriteCount;

    // First 429 on K1 rotates to K2 and writes once.
    Assert.True(await service.ReportFailureAsync(ApiKeyProvider.SingaporeNea, "nea-key-1", ApiKeyFailureKind.QuotaCooldown));
    Assert.Equal(writesBefore + 1, settings.WriteCount);
    Assert.Equal("nea-key-2", await service.GetActiveKeyAsync(ApiKeyProvider.SingaporeNea));

    // Second parallel 429 on K1 does NOT write again.
    Assert.True(await service.ReportFailureAsync(ApiKeyProvider.SingaporeNea, "nea-key-1", ApiKeyFailureKind.QuotaCooldown));
    Assert.Equal(writesBefore + 1, settings.WriteCount);
    Assert.Equal("nea-key-2", await service.GetActiveKeyAsync(ApiKeyProvider.SingaporeNea));
  }

  [Fact]
  public async Task PlaceResolutionFailure_ReportsLoadedGoogleMapsKeyRatherThanPendingUnreloadedKey()
  {
    var clock = new FakeClock(DateTimeOffset.UtcNow);
    var settings = new FakeUserSettingsService();
    using var rotation = CreateService(settings, clock, defaultGoogleMaps: "default-gm");

    Assert.Null(await rotation.AddKeyAsync(ApiKeyProvider.GoogleMaps, "Old", "old-bad-key"));
    rotation.RecordGoogleMapsBootstrapped("old-bad-key");

    // User adds a brand new key and rotates to it without reloading the page yet.
    Assert.Null(await rotation.AddKeyAsync(ApiKeyProvider.GoogleMaps, "New", "new-good-key"));
    await rotation.RotateNextAsync(ApiKeyProvider.GoogleMaps);
    Assert.Equal("new-good-key", await rotation.GetActiveKeyAsync(ApiKeyProvider.GoogleMaps));

    var jsModule = new Mock<IJSObjectReference>();
    jsModule.Setup(m => m.InvokeAsync<GeocodeResult?>("geocodePlaceName", It.IsAny<CancellationToken>(), It.IsAny<object?[]>()))
      .ThrowsAsync(new JSException("Geocode failed: REQUEST_DENIED"));
    var jsRuntime = new Mock<IJSRuntime>();
    jsRuntime.Setup(j => j.InvokeAsync<IJSObjectReference>("import", It.IsAny<CancellationToken>(), It.IsAny<object?[]>()))
      .ReturnsAsync(jsModule.Object);

    var config = new ConfigurationBuilder().Build();
    await using var placeService = new PlaceResolutionService(
      config,
      Mock.Of<IWeatherStationCatalogService>(),
      jsRuntime.Object,
      apiKeyRotation: rotation);

    await placeService.GeocodeAsync("KLCC");

    var snapshot = await rotation.GetProviderSnapshotAsync(ApiKeyProvider.GoogleMaps);
    Assert.Equal(ApiKeyEntryStatus.AuthFailed, snapshot.Entries.Single(e => e.Key == "old-bad-key").Status);
    Assert.Equal(ApiKeyEntryStatus.Active, snapshot.Entries.Single(e => e.Key == "new-good-key").Status);
  }

  private static ApiKeyRotationService CreateService(
    IUserSettingsService userSettings,
    FakeClock clock,
    string? defaultGoogleMaps = null,
    string? defaultOpenWeather = null,
    IJSRuntime? jsRuntime = null)
  {
    var config = new ConfigurationBuilder()
      .AddInMemoryCollection(new Dictionary<string, string?>
      {
        ["GoogleMaps:ApiKey"] = defaultGoogleMaps ?? string.Empty,
        ["OpenWeatherMap:ApiKey"] = defaultOpenWeather ?? string.Empty
      })
      .Build();
    return new ApiKeyRotationService(config, userSettings, jsRuntime, utcNow: () => clock.UtcNow);
  }

  private sealed class FakeClock(DateTimeOffset initial)
  {
    public DateTimeOffset UtcNow { get; private set; } = initial;
    public void Advance(TimeSpan delta) => UtcNow += delta;
  }

  private sealed class FakeUserSettingsService : IUserSettingsService
  {
    private UserSettings _settings = new();

    public int WriteCount { get; private set; }
    public string? SyncError => null;
    public event Action? SyncStatusChanged { add { } remove { } }
    public event Action<UserSettings>? SettingsChanged;

    public void ResetBackingSettings(UserSettings next) => _settings = next;

    public Task<UserSettings> GetSettingsAsync() => Task.FromResult(_settings);
    public Task UpdateThemeAsync(string theme) => Task.CompletedTask;
    public Task UpdateLanguageAsync(string language) => Task.CompletedTask;
    public Task UpdateHasSeenWelcomeAsync(bool hasSeen) => Task.CompletedTask;
    public Task UpdateFavoriteRoutesAsync(IReadOnlyList<FavoriteRoute> favoriteRoutes) => Task.CompletedTask;
    public Task UpdateFavoritePlacesAsync(IReadOnlyList<FavoritePlace> favoritePlaces) => Task.CompletedTask;
    public Task UpdateWeatherComfortAsync(WeatherComfortSettings weatherComfort) => Task.CompletedTask;
    public Task<bool> HasGuestApiKeysAsync() => Task.FromResult(false);
    public Task<bool> ImportGuestApiKeysAsync() => Task.FromResult(false);

    public Task UpdateApiKeysAsync(ApiKeyRotationSettings apiKeys)
    {
      WriteCount++;
      _settings = _settings with { ApiKeys = ApiKeyRotationSettings.DeepCopy(apiKeys) };
      SettingsChanged?.Invoke(_settings);
      return Task.CompletedTask;
    }
  }
}
