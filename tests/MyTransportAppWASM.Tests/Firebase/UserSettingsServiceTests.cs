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
    Assert.Equal(UserSettings.MaxFavoriteRoutes, saved.FavoriteRoutes!.Count);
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
    Assert.Equal(UserSettings.MaxFavoriteRoutes, reloaded.FavoriteRoutes!.Count);
    Assert.Equal("KL Sentral", reloaded.FavoriteRoutes[0].Origin);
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
        (string Uid, UserSettings Value)[]? cloud = null)
    {
      Js = new SettingsJsRuntime { FailReads = failReads, FailWrites = failWrites };
      foreach (var (k, v) in cloud ?? []) Js.Cloud[k] = v;
      _firebase = new FirebaseClientService(Js);
      _auth = new FirebaseAuthSessionService(_firebase);
      if (startUser) SetUser(uid);
      Settings = new UserSettingsService(new BrowserStorageService(Js), _auth, _firebase);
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
    public Dictionary<string, string> Storage { get; } = new();
    public List<string> StorageReads { get; } = new();
    public Dictionary<string, UserSettings> Cloud { get; } = new();
    public List<string> Writes { get; } = new();
    public bool FailReads { get; set; }
    public bool FailWrites { get; set; }
    public Func<string, Task>? BeforeRead { get; set; }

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
                FavoriteRoutes = settings.FavoriteRoutes?.Select(r => r with { }).ToList()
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
                FavoriteRoutes = fullSettings.FavoriteRoutes?.Select(r => r with { }).ToList()
              };
            }
            else
            {
              var patch = Assert.IsType<Dictionary<string, object>>(args[1]);
              var saved = owner.Cloud.GetValueOrDefault(key) ?? new UserSettings();
              foreach (var (field, fieldValue) in patch)
              {
                saved = field switch
                {
                  "theme" => saved with { Theme = (string)fieldValue },
                  "language" => saved with { Language = (string)fieldValue },
                  "hasSeenWelcome" => saved with { HasSeenWelcome = (bool)fieldValue },
                  "defaultLocation" => saved with { DefaultLocation = (UserLocation)fieldValue },
                  "favoriteRoutes" => saved with { FavoriteRoutes = ((IReadOnlyList<FavoriteRoute>)fieldValue).Select(r => r with { }).ToList() },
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
