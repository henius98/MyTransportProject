using Microsoft.JSInterop;

namespace MyTransportAppWASM.Tests;

public class UserSettingsServiceTests
{
  [Fact]
  public async Task LoginLoadsCloudPreferences_AndLogoutRestoresGuest()
  {
    await using var h = new SettingsHarness(uid: null, cloud: [("alice", new() { Theme = "light", Language = "ms-MY" })]);
    await h.Settings.UpdateThemeAsync("dark");
    await h.Settings.UpdateLanguageAsync("zh-CN");

    h.SetUser("alice");
    Assert.Equal("ms-MY", (await h.Settings.GetSettingsAsync()).Language);
    await h.Settings.UpdateThemeAsync("dark");
    Assert.Equal("dark", h.Js.Cloud["alice"].Theme);
    Assert.Equal("ms-MY", h.Js.Cloud["alice"].Language);

    h.SetUser(null);
    Assert.Equal("zh-CN", (await h.Settings.GetSettingsAsync()).Language);
    Assert.Equal("dark", (await h.Settings.GetSettingsAsync()).Theme);
  }

  [Fact]
  public async Task NewAccountDoesNotInheritAnotherAccountsSettings_OrWriteOnRead()
  {
    await using var h = new SettingsHarness(cloud: [("alice", new() { Language = "ms-MY", HasSeenWelcome = true })]);
    await h.Settings.GetSettingsAsync();
    h.SetUser("bob");

    var bob = await h.Settings.GetSettingsAsync();
    Assert.Null(bob.Language);
    Assert.Null(bob.HasSeenWelcome);
    Assert.Empty(h.Js.Writes);
    await h.Settings.UpdateLanguageAsync("en-US");
    Assert.Equal("ms-MY", h.Js.Cloud["alice"].Language);
    Assert.Equal("en-US", h.Js.Cloud["bob"].Language);
  }

  [Fact]
  public async Task FailedCloudReadUsesOnlyThatAccountsCache_AndNeverOverwritesCloud()
  {
    await using var h = new SettingsHarness(cloud: [("alice", new() { Language = "ms-MY" })]);
    await h.Settings.GetSettingsAsync();

    h.SetUser(null);
    h.Js.FailReads = true;
    h.SetUser("bob");
    Assert.Null((await h.Settings.GetSettingsAsync()).Language);
    Assert.NotNull(h.Settings.SyncError);

    h.SetUser("alice");
    Assert.Equal("ms-MY", (await h.Settings.GetSettingsAsync()).Language);
    Assert.Empty(h.Js.Writes);
  }

  [Fact]
  public async Task FailedWriteKeepsLocalPreferencesAndReportsSyncFailure()
  {
    await using var h = new SettingsHarness(failWrites: true);
    await h.Settings.UpdateThemeAsync("light");
    Assert.NotNull(h.Settings.SyncError);
    Assert.Contains("light", h.Js.Storage["preferences:user:alice"]);

    h.Js.FailWrites = false;
    await h.Settings.UpdateThemeAsync("light");
    await h.Settings.UpdateLanguageAsync("ms-MY");
    Assert.Null(h.Settings.SyncError);
    Assert.Equal("light", h.Js.Cloud["alice"].Theme);
  }

  [Fact]
  public async Task AccountSwitchDuringCloudReadDiscardsOldResult()
  {
    await using var h = new SettingsHarness(cloud: [("alice", new() { Language = "ms-MY" }), ("bob", new() { Language = "en-US" })]);
    var (started, resume) = h.PauseRead("alice");

    var pending = h.Settings.GetSettingsAsync();
    await started.Task;
    h.SetUser("bob");
    resume.SetResult();

    Assert.Equal("en-US", (await pending).Language);
    Assert.Equal("en-US", (await h.Settings.GetSettingsAsync()).Language);
    Assert.Empty(h.Js.Writes);
  }

  [Fact]
  public async Task AccountSwitchDuringPreferenceUpdateDoesNotWriteToNewAccount()
  {
    await using var h = new SettingsHarness(cloud: [("alice", new() { Theme = "dark" }), ("bob", new() { Theme = "dark" })]);
    var (started, resume) = h.PauseRead("alice");

    var pending = h.Settings.UpdateThemeAsync("light");
    await started.Task;
    h.SetUser("bob");
    resume.SetResult();
    await pending;

    Assert.Empty(h.Js.Writes);
    Assert.Equal("dark", h.Js.Cloud["bob"].Theme);
  }

  [Fact]
  public async Task EditingAfterFailedReadPreservesUnrelatedCloudFields()
  {
    await using var h = new SettingsHarness(failReads: true, cloud: [("alice", new() { Language = "ms-MY", HasSeenWelcome = true })]);

    await h.Settings.UpdateThemeAsync("light");

    Assert.Equal("light", h.Js.Cloud["alice"].Theme);
    Assert.Equal("ms-MY", h.Js.Cloud["alice"].Language);
    Assert.True(h.Js.Cloud["alice"].HasSeenWelcome);
  }

  [Fact]
  public async Task ConcurrentPreferenceChangesPreserveBothFields()
  {
    await using var h = new SettingsHarness();
    await Task.WhenAll(h.Settings.UpdateThemeAsync("light"), h.Settings.UpdateLanguageAsync("zh-CN"));
    Assert.Equal("light", h.Js.Cloud["alice"].Theme);
    Assert.Equal("zh-CN", h.Js.Cloud["alice"].Language);
  }

  [Fact]
  public async Task GuestInitializationSeedsThemeOnly_AndIgnoresLegacyPreferenceKeys()
  {
    await using var h = new SettingsHarness(uid: null);
    h.Js.Storage["theme-mode-global"] = "light";
    h.Js.Storage["user_language"] = "ms-MY";
    h.Js.Storage["hasSeenWelcome"] = "true";
    h.Js.Storage["custom_lat"] = "3.139";
    h.Js.Storage["custom_lng"] = "101.6869";

    var settings = await h.Settings.GetSettingsAsync();

    Assert.Equal("light", settings.Theme);
    Assert.Null(settings.Language);
    Assert.Null(settings.HasSeenWelcome);
    Assert.Null(settings.DefaultLocation);
    Assert.Equal(["preferences:guest", "theme-mode-global"], h.Js.StorageReads);
    Assert.True(h.Js.Storage.ContainsKey("preferences:guest"));
  }

  [Fact]
  public async Task DisposeDuringAuthStateChange_DoesNotThrowObjectDisposedException()
  {
    await using var h = new SettingsHarness(startUser: false);
    var (enteredRead, releaseRead) = h.PauseRead();

    h.SetUser("alice");
    var readTask = h.Settings.GetSettingsAsync();
    await enteredRead.Task;

    h.SetUser(null);
    h.Settings.Dispose();
    releaseRead.TrySetResult();

    await readTask;
    await Assert.ThrowsAsync<ObjectDisposedException>(() => h.Settings.GetSettingsAsync());
  }

  [Fact]
  public async Task FavoriteRoutes_PersistPerAccount_AndLoadOnSecondDevice()
  {
    var guestRoute = new FavoriteRoute
    {
      Id = "fav-guest",
      Origin = "Pasar Seni",
      Destination = "KLCC",
      TravelMode = "TRANSIT",
      LineSummary = "KJ",
      BoardingStop = "Pasar Seni"
    };
    var aliceCloudRoute = new FavoriteRoute
    {
      Id = "fav-alice-1",
      Origin = "KL Sentral",
      Destination = "Mid Valley",
      TravelMode = "TRANSIT",
      LineSummary = "KTM",
      BoardingStop = "KL Sentral"
    };
    var aliceNewRoute = new FavoriteRoute
    {
      Id = "fav-alice-2",
      Origin = "UIAM Gombak",
      Destination = "KLCC",
      TravelMode = "TRANSIT",
      LineSummary = "200 → KJ",
      BoardingStop = "UIAM"
    };

    await using var deviceOne = new SettingsHarness(
        uid: null,
        cloud: [("alice", new() { Theme = "light", FavoriteRoutes = [aliceCloudRoute] })]);

    await deviceOne.Settings.UpdateFavoriteRoutesAsync([guestRoute]);
    Assert.Single((await deviceOne.Settings.GetSettingsAsync()).FavoriteRoutes!);

    deviceOne.SetUser("alice");
    var loadedAlice = await deviceOne.Settings.GetSettingsAsync();
    Assert.Equal(["fav-alice-1"], loadedAlice.FavoriteRoutes!.Select(r => r.Id).ToArray());

    await deviceOne.Settings.UpdateFavoriteRoutesAsync([aliceNewRoute, aliceCloudRoute]);
    Assert.Equal("light", deviceOne.Js.Cloud["alice"].Theme);
    Assert.Equal(["fav-alice-2", "fav-alice-1"], deviceOne.Js.Cloud["alice"].FavoriteRoutes!.Select(r => r.Id).ToArray());

    // Simulate a second device signing in to the same account with an empty local cache.
    await using var deviceTwo = new SettingsHarness(
        uid: "alice",
        cloud: [("alice", deviceOne.Js.Cloud["alice"])]);
    var syncedOnDeviceTwo = await deviceTwo.Settings.GetSettingsAsync();
    Assert.Equal(["fav-alice-2", "fav-alice-1"], syncedOnDeviceTwo.FavoriteRoutes!.Select(r => r.Id).ToArray());

    deviceOne.SetUser(null);
    var restoredGuest = await deviceOne.Settings.GetSettingsAsync();
    Assert.Equal(["fav-guest"], restoredGuest.FavoriteRoutes!.Select(r => r.Id).ToArray());
  }

  [Fact]
  public async Task UpdateFavoriteRoutesAsync_NormalizesDeduplicatesCapsAndReturnsDefensiveCopies()
  {
    await using var h = new SettingsHarness();
    var inputs = new List<FavoriteRoute>
    {
      new() { Id = "", Origin = "A", Destination = "B" },
      new() { Id = "fav-1", Origin = "  KL Sentral  ", Destination = "  KLCC ", TravelMode = "INVALID", LineSummary = "  KJ  ", BoardingStop = "   " },
      new() { Id = "FAV-1", Origin = "Duplicate", Destination = "Ignored" },
    };
    for (var i = 2; i <= 15; i++)
    {
      inputs.Add(new FavoriteRoute
      {
        Id = $"fav-{i}",
        Origin = $"Origin {i}",
        Destination = $"Destination {i}",
        TravelMode = "TRANSIT"
      });
    }

    await h.Settings.UpdateFavoriteRoutesAsync(inputs);

    var saved = await h.Settings.GetSettingsAsync();
    Assert.NotNull(saved.FavoriteRoutes);
    Assert.Equal(UserSettingsOptions.Default.MaxFavoriteRoutes, saved.FavoriteRoutes!.Count);
    Assert.Equal("fav-1", saved.FavoriteRoutes[0].Id);
    Assert.Equal("KL Sentral", saved.FavoriteRoutes[0].Origin);
    Assert.Equal("KLCC", saved.FavoriteRoutes[0].Destination);
    Assert.Equal("TRANSIT", saved.FavoriteRoutes[0].TravelMode);
    Assert.Equal("KJ", saved.FavoriteRoutes[0].LineSummary);
    Assert.Null(saved.FavoriteRoutes[0].BoardingStop);

    // Mutating the returned list or item must not corrupt cached settings.
    saved.FavoriteRoutes[0].Origin = "Mutated";
    saved.FavoriteRoutes.Clear();

    var reloaded = await h.Settings.GetSettingsAsync();
    Assert.Equal(UserSettingsOptions.Default.MaxFavoriteRoutes, reloaded.FavoriteRoutes!.Count);
    Assert.Equal("KL Sentral", reloaded.FavoriteRoutes[0].Origin);
  }

  [Fact]
  public async Task FailedFavoriteRouteSync_SurvivesReload_MergesWithCloud_AndFlushesWhenConnected()
  {
    var favorite = new FavoriteRoute
    {
      Id = "fav-kj",
      Origin = "KL Sentral",
      Destination = "KLCC",
      TravelMode = "TRANSIT",
      LineSummary = "KJ",
      BoardingStop = "KL Sentral"
    };

    var storage = new Dictionary<string, string>();
    var cloud = new Dictionary<string, UserSettings>
    {
      ["alice"] = new() { Theme = "light", Language = "ms-MY" }
    };

    // Session 1: Save favorite route while cloud write fails (e.g., offline or rejected).
    await using (var session1 = new SettingsHarness(
        uid: "alice",
        failWrites: true,
        sharedStorage: storage,
        sharedCloud: cloud))
    {
      await session1.Settings.UpdateFavoriteRoutesAsync([favorite]);
      Assert.NotNull(session1.Settings.SyncError);
      Assert.Contains("sync automatically", session1.Settings.SyncError);
      Assert.True(storage.ContainsKey("preferences:pending:user:alice"));
      Assert.True(session1.Js.OnlineListenerAttached);
    }

    // Another device updates Theme in cloud while this device's favorite route is still pending.
    cloud["alice"] = cloud["alice"] with { Theme = "dark" };

    // Session 2 (reload while writes still fail): favorite route must survive reload AND adopt cloud Theme.
    await using (var session2 = new SettingsHarness(
        uid: "alice",
        failWrites: true,
        sharedStorage: storage,
        sharedCloud: cloud))
    {
      var loaded = await session2.Settings.GetSettingsAsync();
      Assert.Equal("dark", loaded.Theme);
      Assert.Equal("ms-MY", loaded.Language);
      Assert.Single(loaded.FavoriteRoutes!);
      Assert.Equal("fav-kj", loaded.FavoriteRoutes![0].Id);
      Assert.NotNull(session2.Settings.SyncError);
      Assert.True(storage.ContainsKey("preferences:pending:user:alice"));
    }

    // Session 3 (reload once cloud writes succeed): pending field flushes and pending marker clears.
    await using (var session3 = new SettingsHarness(
        uid: "alice",
        failWrites: false,
        sharedStorage: storage,
        sharedCloud: cloud))
    {
      var loaded = await session3.Settings.GetSettingsAsync();
      Assert.Equal("dark", loaded.Theme);
      Assert.Equal("ms-MY", loaded.Language);
      Assert.Single(loaded.FavoriteRoutes!);
      Assert.Equal("fav-kj", loaded.FavoriteRoutes![0].Id);
      Assert.Null(session3.Settings.SyncError);
      Assert.False(storage.ContainsKey("preferences:pending:user:alice"));
      Assert.False(session3.Js.OnlineListenerAttached);

      Assert.Single(session3.Js.WritePatches);
      Assert.Equal(["favoriteRoutes"], session3.Js.WritePatches[0].Keys.ToArray());
      Assert.Equal("dark", cloud["alice"].Theme);
      Assert.Equal("ms-MY", cloud["alice"].Language);
      Assert.Single(cloud["alice"].FavoriteRoutes!);
      Assert.Equal("fav-kj", cloud["alice"].FavoriteRoutes![0].Id);
    }
  }

  [Fact]
  public async Task BrowserOnlineEvent_FlushesMultiplePendingFieldsInOneWrite_AndClearsSyncError()
  {
    var favorite = new FavoriteRoute
    {
      Id = "fav-400",
      Origin = "Maluri",
      Destination = "Bukit Bintang",
      TravelMode = "TRANSIT",
      LineSummary = "400"
    };

    await using var h = new SettingsHarness(
        uid: "alice",
        failWrites: true,
        cloud: [("alice", new() { Theme = "light", Language = "en-US" })]);

    await h.Settings.UpdateThemeAsync("dark");
    await h.Settings.UpdateFavoriteRoutesAsync([favorite]);
    Assert.NotNull(h.Settings.SyncError);
    Assert.True(h.Js.OnlineListenerAttached);

    // Another device updates Language while this device is offline.
    h.Js.Cloud["alice"] = h.Js.Cloud["alice"] with { Language = "zh-CN" };
    h.Js.FailWrites = false;

    var syncCleared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    h.Settings.SyncStatusChanged += () =>
    {
      if (h.Settings.SyncError is null) syncCleared.TrySetResult();
    };

    h.Js.TriggerOnline();
    await syncCleared.Task.WaitAsync(TimeSpan.FromSeconds(5));

    Assert.Null(h.Settings.SyncError);
    Assert.False(h.Js.OnlineListenerAttached);
    Assert.False(h.Js.Storage.ContainsKey("preferences:pending:user:alice"));
    Assert.Single(h.Js.WritePatches);
    Assert.Equal(["favoriteRoutes", "theme"], h.Js.WritePatches[0].Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());

    Assert.Equal("dark", h.Js.Cloud["alice"].Theme);
    Assert.Equal("zh-CN", h.Js.Cloud["alice"].Language);
    Assert.Single(h.Js.Cloud["alice"].FavoriteRoutes!);

    var current = await h.Settings.GetSettingsAsync();
    Assert.Equal("dark", current.Theme);
    Assert.Equal("zh-CN", current.Language);
    Assert.Single(current.FavoriteRoutes!);
  }

  [Fact]
  public async Task PendingChanges_StayIsolatedAcrossSignOut_AndSyncOnNextSignIn()
  {
    var favorite = new FavoriteRoute
    {
      Id = "fav-alice",
      Origin = "Titiwangsa",
      Destination = "Miharja",
      TravelMode = "TRANSIT",
      LineSummary = "AGL"
    };

    await using var h = new SettingsHarness(
        uid: "alice",
        failWrites: true,
        cloud: [("alice", new() { Theme = "light" }), ("bob", new() { Theme = "dark" })]);

    await h.Settings.UpdateFavoriteRoutesAsync([favorite]);
    Assert.True(h.Js.Storage.ContainsKey("preferences:pending:user:alice"));
    Assert.True(h.Js.OnlineListenerAttached);

    // Sign out -> guest does not see Alice's favorite route and listener detaches.
    h.SetUser(null);
    var guest = await h.Settings.GetSettingsAsync();
    Assert.Null(guest.FavoriteRoutes);
    Assert.False(h.Js.OnlineListenerAttached);

    // Bob signs in -> Bob does not see Alice's pending changes and writes nothing.
    h.Js.FailWrites = false;
    h.SetUser("bob");
    var bob = await h.Settings.GetSettingsAsync();
    Assert.Null(bob.FavoriteRoutes);
    Assert.Empty(h.Js.Writes);

    // Alice signs back in -> Alice's pending favorite route flushes automatically.
    h.SetUser("alice");
    var alice = await h.Settings.GetSettingsAsync();
    Assert.Single(alice.FavoriteRoutes!);
    Assert.Equal("fav-alice", alice.FavoriteRoutes![0].Id);
    Assert.Single(h.Js.Cloud["alice"].FavoriteRoutes!);
    Assert.False(h.Js.Storage.ContainsKey("preferences:pending:user:alice"));
    Assert.Null(h.Settings.SyncError);
  }

  [Fact]
  public async Task NewAccountWithPendingOfflineWrite_CreatesCloudDocOnReload()
  {
    var favorite = new FavoriteRoute
    {
      Id = "fav-first",
      Origin = "Taman Melati",
      Destination = "Taman Miharja",
      TravelMode = "TRANSIT",
      LineSummary = "KJL → AGL"
    };

    var storage = new Dictionary<string, string>();
    var cloud = new Dictionary<string, UserSettings>();

    await using (var offlineSession = new SettingsHarness(
        uid: "alice",
        failReads: true,
        failWrites: true,
        sharedStorage: storage,
        sharedCloud: cloud))
    {
      await offlineSession.Settings.UpdateFavoriteRoutesAsync([favorite]);
      Assert.NotNull(offlineSession.Settings.SyncError);
    }

    await using (var onlineSession = new SettingsHarness(
        uid: "alice",
        failReads: false,
        failWrites: false,
        sharedStorage: storage,
        sharedCloud: cloud))
    {
      var loaded = await onlineSession.Settings.GetSettingsAsync();
      Assert.Single(loaded.FavoriteRoutes!);
      Assert.Equal("fav-first", loaded.FavoriteRoutes![0].Id);
      Assert.Null(onlineSession.Settings.SyncError);
      Assert.True(cloud.ContainsKey("alice"));
      Assert.Single(cloud["alice"].FavoriteRoutes!);
      Assert.False(storage.ContainsKey("preferences:pending:user:alice"));
    }
  }

  [Fact]
  public async Task SecondTabSave_PreservesOtherTabsPendingLocalChange()
  {
    var favorite = new FavoriteRoute
    {
      Id = "fav-tab-b",
      Origin = "KL Sentral",
      Destination = "KLCC",
      TravelMode = "TRANSIT",
      LineSummary = "KJ"
    };

    var storage = new Dictionary<string, string>();
    var cloud = new Dictionary<string, UserSettings>
    {
      ["alice"] = new() { Theme = "light", Language = "en-US" }
    };

    await using var tabA = new SettingsHarness(
        uid: "alice",
        failWrites: false,
        sharedStorage: storage,
        sharedCloud: cloud);
    await using var tabB = new SettingsHarness(
        uid: "alice",
        failWrites: false,
        sharedStorage: storage,
        sharedCloud: cloud);

    // Both tabs warm their in-memory caches with the initial cloud settings.
    Assert.Equal("light", (await tabA.Settings.GetSettingsAsync()).Theme);
    Assert.Equal("light", (await tabB.Settings.GetSettingsAsync()).Theme);

    // Tab A edits Theme while offline / write fails -> saved locally + marked pending.
    tabA.Js.FailWrites = true;
    await tabA.Settings.UpdateThemeAsync("dark");
    Assert.True(storage.ContainsKey("preferences:pending:user:alice"));

    // Tab B (holding stale Theme = "light" in memory) saves a favorite route once connected.
    await tabB.Settings.UpdateFavoriteRoutesAsync([favorite]);

    Assert.Equal("dark", cloud["alice"].Theme);
    Assert.Single(cloud["alice"].FavoriteRoutes!);
    Assert.Equal("fav-tab-b", cloud["alice"].FavoriteRoutes![0].Id);
    Assert.False(storage.ContainsKey("preferences:pending:user:alice"));
    Assert.Equal("dark", (await tabB.Settings.GetSettingsAsync()).Theme);
  }

  [Fact]
  public async Task MissingOrCorruptLocalCache_WithPendingMarker_DoesNotWipeCloudPreferences()
  {
    var cloudFavorite = new FavoriteRoute
    {
      Id = "fav-cloud",
      Origin = "Pasar Seni",
      Destination = "KLCC",
      TravelMode = "TRANSIT",
      LineSummary = "KJ"
    };

    // Case 1: Corrupt local settings JSON with an orphaned pending marker.
    var corruptStorage = new Dictionary<string, string>
    {
      ["preferences:user:alice"] = "{not-valid-json",
      ["preferences:pending:user:alice"] = """["favoriteRoutes"]"""
    };
    var cloud = new Dictionary<string, UserSettings>
    {
      ["alice"] = new() { Theme = "dark", FavoriteRoutes = [cloudFavorite] }
    };

    await using (var h = new SettingsHarness(
        uid: "alice",
        sharedStorage: corruptStorage,
        sharedCloud: cloud))
    {
      var loaded = await h.Settings.GetSettingsAsync();
      Assert.Single(loaded.FavoriteRoutes!);
      Assert.Equal("fav-cloud", loaded.FavoriteRoutes![0].Id);
      Assert.Empty(h.Js.Writes);
      Assert.Single(cloud["alice"].FavoriteRoutes!);
      Assert.False(corruptStorage.ContainsKey("preferences:pending:user:alice"));
      Assert.Null(h.Settings.SyncError);
    }

    // Case 2: Valid local JSON missing the pending field (e.g. quota failure skipped settings write).
    var partialStorage = new Dictionary<string, string>
    {
      ["preferences:user:alice"] = """{"theme":"light"}""",
      ["preferences:pending:user:alice"] = """["favoriteRoutes"]"""
    };

    await using (var h = new SettingsHarness(
        uid: "alice",
        sharedStorage: partialStorage,
        sharedCloud: cloud))
    {
      var loaded = await h.Settings.GetSettingsAsync();
      Assert.Single(loaded.FavoriteRoutes!);
      Assert.Equal("fav-cloud", loaded.FavoriteRoutes![0].Id);
      Assert.Empty(h.Js.Writes);
      Assert.Single(cloud["alice"].FavoriteRoutes!);
      Assert.False(partialStorage.ContainsKey("preferences:pending:user:alice"));
      Assert.Null(h.Settings.SyncError);
    }
  }

  [Fact]
  public async Task FavoritePlaces_PersistLocallyAndSyncToCloudWhenReconnected()
  {
    var storage = new Dictionary<string, string>();
    var cloud = new Dictionary<string, UserSettings>();
    var place = new FavoritePlace
    {
      Id = FavoritePlace.KindHome,
      Kind = FavoritePlace.KindHome,
      Label = "Home",
      Address = "123 Jalan Ampang, Kuala Lumpur",
      Latitude = 3.157,
      Longitude = 101.712
    };

    await using (var offlineSession = new SettingsHarness(
        uid: "alice",
        failWrites: true,
        sharedStorage: storage,
        sharedCloud: cloud))
    {
      await offlineSession.Settings.UpdateFavoritePlacesAsync([place]);

      Assert.NotNull(offlineSession.Settings.SyncError);
      Assert.Empty(cloud);
    }

    await using (var onlineSession = new SettingsHarness(
        uid: "alice",
        sharedStorage: storage,
        sharedCloud: cloud))
    {
      var loaded = await onlineSession.Settings.GetSettingsAsync();

      Assert.Null(onlineSession.Settings.SyncError);
      Assert.Single(loaded.FavoritePlaces!);
      Assert.Equal("home", loaded.FavoritePlaces![0].Id);
      Assert.Equal("123 Jalan Ampang, Kuala Lumpur", loaded.FavoritePlaces![0].Address);
      Assert.Single(cloud["alice"].FavoritePlaces!);
    }
  }

  [Fact]
  public async Task WeatherComfort_NormalizesDefensivelyClonesAndSyncsWhenReconnected()
  {
    var storage = new Dictionary<string, string>();
    var cloud = new Dictionary<string, UserSettings>
    {
      ["alice"] = new() { Theme = "light" }
    };

    await using (var offlineSession = new SettingsHarness(
        uid: "alice",
        failWrites: true,
        sharedStorage: storage,
        sharedCloud: cloud))
    {
      await offlineSession.Settings.UpdateWeatherComfortAsync(new WeatherComfortSettings
      {
        TemperatureC = 62.76,
        RainChancePercent = -12
      });

      var saved = await offlineSession.Settings.GetSettingsAsync();
      Assert.NotNull(saved.WeatherComfort);
      Assert.Equal(WeatherComfortSettings.MaxTemperatureC, saved.WeatherComfort!.TemperatureC);
      Assert.Equal(WeatherComfortSettings.MinRainChancePercent, saved.WeatherComfort.RainChancePercent);
      Assert.NotNull(offlineSession.Settings.SyncError);

      // Mutating returned object must not affect cached settings.
      saved.WeatherComfort.TemperatureC = 10.0;
      var reread = await offlineSession.Settings.GetSettingsAsync();
      Assert.Equal(WeatherComfortSettings.MaxTemperatureC, reread.WeatherComfort!.TemperatureC);
    }

    // Cloud updates an unrelated field while weatherComfort is pending.
    cloud["alice"] = cloud["alice"] with { Theme = "dark" };

    await using (var onlineSession = new SettingsHarness(
        uid: "alice",
        sharedStorage: storage,
        sharedCloud: cloud))
    {
      var merged = await onlineSession.Settings.GetSettingsAsync();
      Assert.Null(onlineSession.Settings.SyncError);
      Assert.Equal("dark", merged.Theme);
      Assert.NotNull(merged.WeatherComfort);
      Assert.Equal(WeatherComfortSettings.MaxTemperatureC, merged.WeatherComfort!.TemperatureC);
      Assert.Equal(WeatherComfortSettings.MinRainChancePercent, merged.WeatherComfort.RainChancePercent);
      Assert.Equal(WeatherComfortSettings.MaxTemperatureC, cloud["alice"].WeatherComfort!.TemperatureC);
      Assert.Equal(WeatherComfortSettings.MinRainChancePercent, cloud["alice"].WeatherComfort!.RainChancePercent);
    }
  }

  [Fact]
  public async Task UpdateApiKeysAsync_SyncsToFirestoreAndImportGuestKeysMergesAndClearsGuest()
  {
    await using var h = new SettingsHarness(uid: null);

    await h.Settings.UpdateApiKeysAsync(new ApiKeyRotationSettings
    {
      OpenWeatherMap = new ApiKeyProviderSettings
      {
        ActiveKeyId = "g1",
        Entries =
        [
          new UserApiKeyEntry { Id = "g1", Label = "Guest OWM", Key = "guest-owm-key-1", Enabled = true },
          new UserApiKeyEntry { Id = "g2", Label = "Guest OWM 2", Key = "guest-owm-key-2", Enabled = true }
        ]
      }
    });

    h.SetUser("alice");
    await h.Settings.UpdateApiKeysAsync(new ApiKeyRotationSettings
    {
      OpenWeatherMap = new ApiKeyProviderSettings
      {
        ActiveKeyId = "a1",
        Entries =
        [
          new UserApiKeyEntry { Id = "a1", Label = "Alice OWM", Key = "guest-owm-key-1", Enabled = true }
        ]
      }
    });

    Assert.True(await h.Settings.HasGuestApiKeysAsync());
    Assert.True(await h.Settings.ImportGuestApiKeysAsync());
    Assert.False(await h.Settings.HasGuestApiKeysAsync());

    var aliceKeys = h.Js.Cloud["alice"].ApiKeys!.OpenWeatherMap!.Entries!;
    Assert.Equal(2, aliceKeys.Count);
    Assert.Equal("guest-owm-key-1", aliceKeys[0].Key);
    Assert.Equal("guest-owm-key-2", aliceKeys[1].Key);

    // Verify JSON wire payload matches firestore.rules allowed keys (no stray computed properties like hasAnyEntries).
    var wireJson = System.Text.Json.JsonSerializer.Serialize(
      h.Js.WritePatches[^1],
      System.Text.Json.JsonSerializerOptions.Web);
    using var doc = System.Text.Json.JsonDocument.Parse(wireJson);
    var apiKeysElement = doc.RootElement.GetProperty("apiKeys");
    var allowedProviders = new HashSet<string>(StringComparer.Ordinal) { "googleMaps", "openWeatherMap", "metMalaysia", "singaporeNea" };
    foreach (var prop in apiKeysElement.EnumerateObject())
    {
      Assert.Contains(prop.Name, allowedProviders);
    }
  }

  private sealed class SettingsHarness : IAsyncDisposable
  {
    private readonly FirebaseClientService _firebase;
    private readonly FirebaseAuthSessionService _auth;
    public SettingsJsRuntime Js { get; }
    public UserSettingsService Settings { get; }

    public SettingsHarness(
        string? uid = "alice",
        bool failReads = false,
        bool failWrites = false,
        bool startUser = true,
        (string Uid, UserSettings Value)[]? cloud = null,
        Dictionary<string, string>? sharedStorage = null,
        Dictionary<string, UserSettings>? sharedCloud = null)
    {
      Js = new SettingsJsRuntime(sharedStorage, sharedCloud) { FailReads = failReads, FailWrites = failWrites };
      foreach (var (k, v) in cloud ?? []) Js.Cloud[k] = v;
      _firebase = new FirebaseClientService(Js);
      _auth = new FirebaseAuthSessionService(_firebase);
      if (startUser) SetUser(uid);
      Settings = new UserSettingsService(new BrowserStorageService(Js), _auth, _firebase, Js);
    }

    public void SetUser(string? uid) =>
        _auth.OnAuthStateChanged(uid is null ? null : new FirebaseUser { Uid = uid });

    public (TaskCompletionSource Started, TaskCompletionSource Resume) PauseRead(string? targetUid = null)
    {
      var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      Js.BeforeRead = async uid =>
      {
        if (targetUid is not null && uid != targetUid) return;
        started.TrySetResult();
        await resume.Task;
      };
      return (started, resume);
    }

    public async ValueTask DisposeAsync()
    {
      Settings.Dispose();
      await _auth.DisposeAsync();
      await _firebase.DisposeAsync();
    }
  }

  private sealed class SettingsJsRuntime : IJSRuntime
  {
    private DotNetObjectReference<UserSettingsService>? _onlineRef;

    public SettingsJsRuntime(
        Dictionary<string, string>? storage = null,
        Dictionary<string, UserSettings>? cloud = null)
    {
      Storage = storage ?? new Dictionary<string, string>();
      Cloud = cloud ?? new Dictionary<string, UserSettings>();
    }

    public Dictionary<string, string> Storage { get; }
    public List<string> StorageReads { get; } = new();
    public Dictionary<string, UserSettings> Cloud { get; }
    public List<string> Writes { get; } = new();
    public List<Dictionary<string, object?>> WritePatches { get; } = new();
    public bool OnlineListenerAttached => _onlineRef is not null;
    public bool FailReads { get; set; }
    public bool FailWrites { get; set; }
    public Func<string, Task>? BeforeRead { get; set; }

    public void TriggerOnline() => _onlineRef?.Value.OnBrowserOnline();

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
      if (identifier == "import")
      {
        var modulePath = Assert.IsType<string>(args![0]);
        return ValueTask.FromResult((TValue)(object)new SettingsModule(this, modulePath));
      }

      var key = Assert.IsType<string>(args![0]);
      object? result = null;
      switch (identifier)
      {
        case "localStorage.getItem":
          StorageReads.Add(key);
          Storage.TryGetValue(key, out var value);
          result = value;
          break;
        case "localStorage.setItem":
          Storage[key] = Assert.IsType<string>(args[1]);
          break;
        case "localStorage.removeItem":
          Storage.Remove(key);
          break;
        default:
          throw new InvalidOperationException(identifier);
      }
      return ValueTask.FromResult((TValue)result!);
    }

    private sealed class SettingsModule(SettingsJsRuntime owner, string modulePath) : IJSObjectReference
    {
      public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
          InvokeAsync<TValue>(identifier, CancellationToken.None, args);

      public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
      {
        if (modulePath is "./js/firebase-config.js" or "./js/firebase-auth.js")
          return default!;

        if (modulePath == "./js/browser-connectivity.js")
        {
          if (identifier == "onOnline")
          {
            owner._onlineRef = Assert.IsType<DotNetObjectReference<UserSettingsService>>(args![0]);
            return default!;
          }

          if (identifier == "disposeOnlineListener")
          {
            owner._onlineRef = null;
            return default!;
          }

          throw new InvalidOperationException(identifier);
        }

        Assert.Equal("./js/firebase-firestore.js", modulePath);

        var key = Assert.IsType<string>(args![0]);
        object? result = null;
        switch (identifier)
        {
          case "getUserSettings":
            if (owner.BeforeRead != null) await owner.BeforeRead(key);
            if (owner.FailReads) throw new JSException("Offline");
            if (owner.Cloud.TryGetValue(key, out var settings))
            {
              result = settings with
              {
                DefaultLocation = settings.DefaultLocation is { } loc ? loc with { } : null,
                FavoriteRoutes = settings.FavoriteRoutes?.Select(r => r with { }).ToList(),
                FavoritePlaces = settings.FavoritePlaces?.Select(p => p with { }).ToList(),
                WeatherComfort = settings.WeatherComfort is { } comfort ? comfort with { } : null,
                ApiKeys = ApiKeyRotationSettings.DeepCopy(settings.ApiKeys)
              };
            }
            break;
          case "setUserSettings":
            if (owner.FailWrites) throw new JSException("Permission denied");
            owner.Writes.Add(key);
            if (args[1] is UserSettings fullSettings)
            {
              owner.Cloud[key] = fullSettings with
              {
                DefaultLocation = fullSettings.DefaultLocation is { } loc ? loc with { } : null,
                FavoriteRoutes = fullSettings.FavoriteRoutes?.Select(r => r with { }).ToList(),
                FavoritePlaces = fullSettings.FavoritePlaces?.Select(p => p with { }).ToList(),
                WeatherComfort = fullSettings.WeatherComfort is { } comfort ? comfort with { } : null,
                ApiKeys = ApiKeyRotationSettings.DeepCopy(fullSettings.ApiKeys)
              };
            }
            else
            {
              var patch = Assert.IsType<Dictionary<string, object?>>(args[1]);
              owner.WritePatches.Add(new Dictionary<string, object?>(patch, StringComparer.Ordinal));
              var saved = owner.Cloud.GetValueOrDefault(key) ?? new UserSettings();
              foreach (var (field, fieldValue) in patch)
              {
                saved = field switch
                {
                  "theme" => saved with { Theme = (string?)fieldValue },
                  "language" => saved with { Language = (string?)fieldValue },
                  "hasSeenWelcome" => saved with { HasSeenWelcome = (bool?)fieldValue },
                  "defaultLocation" => saved with { DefaultLocation = (UserLocation?)fieldValue },
                  "favoriteRoutes" => saved with { FavoriteRoutes = ((IReadOnlyList<FavoriteRoute>?)fieldValue)?.Select(r => r with { }).ToList() },
                  "favoritePlaces" => saved with { FavoritePlaces = ((IReadOnlyList<FavoritePlace>?)fieldValue)?.Select(p => p with { }).ToList() },
                  "weatherComfort" => saved with { WeatherComfort = fieldValue is WeatherComfortSettings c ? c with { } : null },
                  "apiKeys" => saved with { ApiKeys = ApiKeyRotationSettings.DeepCopy(fieldValue as ApiKeyRotationSettings) },
                  _ => throw new InvalidOperationException(field)
                };
              }
              owner.Cloud[key] = saved;
            }
            break;
          default:
            throw new InvalidOperationException(identifier);
        }
        return (TValue)result!;
      }

      public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
  }
}
