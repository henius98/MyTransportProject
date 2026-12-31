using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace MyTransportAppWASM.Tests;

public class ApiKeySettingsModalTests : BunitContext
{
  [Fact]
  public async Task AddAndRevealKey_MasksByDefaultAndShowsReloadBannerWhenGoogleMapsLoaded()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    var userSettings = new Mock<IUserSettingsService>();
    var stored = new UserSettings();
    userSettings.Setup(s => s.GetSettingsAsync()).ReturnsAsync(() => stored);
    userSettings.Setup(s => s.UpdateApiKeysAsync(It.IsAny<ApiKeyRotationSettings>()))
      .Callback<ApiKeyRotationSettings>(keys =>
      {
        stored = stored with { ApiKeys = ApiKeyRotationSettings.DeepCopy(keys) };
        userSettings.Raise(s => s.SettingsChanged += null, stored);
      })
      .Returns(Task.CompletedTask);
    userSettings.Setup(s => s.HasGuestApiKeysAsync()).ReturnsAsync(true);

    var config = new ConfigurationBuilder()
      .AddInMemoryCollection(new Dictionary<string, string?>
      {
        ["GoogleMaps:ApiKey"] = "default-gm-key-1234"
      })
      .Build();

    var rotation = new ApiKeyRotationService(config, userSettings.Object);
    rotation.RecordGoogleMapsBootstrapped("default-gm-key-1234");

    var appState = new AppStateService();
    var language = new LanguageService(new HttpClient());
    language.LoadDefaultLanguage();

    Services.AddSingleton(appState);
    Services.AddSingleton<IUserSettingsService>(userSettings.Object);
    Services.AddSingleton<IApiKeyRotationService>(rotation);

    appState.RequestShowApiKeys(ApiKeyProvider.GoogleMaps);

    var cut = Render(builder =>
    {
      builder.OpenComponent<CascadingValue<LanguageService>>(0);
      builder.AddAttribute(1, "Value", language);
      builder.AddAttribute(2, "ChildContent", (RenderFragment)(b2 =>
      {
        b2.OpenComponent<CascadingValue<AuthSessionState>>(0);
        b2.AddAttribute(1, "Value", new AuthSessionState(
          new FirebaseUser { Uid = "alice", DisplayName = "Alice", Email = "alice@example.com" },
          IsInitialized: true));
        b2.AddAttribute(2, "ChildContent", (RenderFragment)(b3 =>
        {
          b3.OpenComponent<ApiKeySettingsModal>(0);
          b3.CloseComponent();
        }));
        b2.CloseComponent();
      }));
      builder.CloseComponent();
    });

    // Guest import banner appears for authenticated user when guest keys exist.
    cut.WaitForAssertion(() => Assert.Contains("Import guest keys", cut.Markup));

    // Add a new Google Maps key.
    cut.FindAll(".apikey-add-form input")[0].Change("Personal GM");
    cut.FindAll(".apikey-add-form input")[1].Change("AIzaSyTestKey9876");
    await cut.Find(".apikey-add-form").SubmitAsync();

    cut.WaitForAssertion(() =>
    {
      Assert.Contains("Personal GM", cut.Markup);
      Assert.Contains("AIza••••9876", cut.Markup);
      Assert.DoesNotContain("AIzaSyTestKey9876", cut.Markup);
      Assert.Contains("Switch key &amp; reload", cut.Markup);
    });

    // Click Show to reveal full key.
    cut.Find(".apikey-item__actions button").Click();
    Assert.Contains("AIzaSyTestKey9876", cut.Markup);
  }

  [Fact]
  public async Task EditUnlabeledKey_DoesNotBakeFallbackDisplayTitleIntoSavedLabel()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    var userSettings = new Mock<IUserSettingsService>();
    var stored = new UserSettings();
    userSettings.Setup(s => s.GetSettingsAsync()).ReturnsAsync(() => stored);
    userSettings.Setup(s => s.UpdateApiKeysAsync(It.IsAny<ApiKeyRotationSettings>()))
      .Callback<ApiKeyRotationSettings>(keys =>
      {
        stored = stored with { ApiKeys = ApiKeyRotationSettings.DeepCopy(keys) };
        userSettings.Raise(s => s.SettingsChanged += null, stored);
      })
      .Returns(Task.CompletedTask);
    userSettings.Setup(s => s.HasGuestApiKeysAsync()).ReturnsAsync(false);

    var config = new ConfigurationBuilder().Build();
    var rotation = new ApiKeyRotationService(config, userSettings.Object);
    await rotation.AddKeyAsync(ApiKeyProvider.OpenWeatherMap, null, "owm-unlabeled-1234");

    var appState = new AppStateService();
    var language = new LanguageService(new HttpClient());
    language.LoadDefaultLanguage();

    Services.AddSingleton(appState);
    Services.AddSingleton<IUserSettingsService>(userSettings.Object);
    Services.AddSingleton<IApiKeyRotationService>(rotation);
    appState.RequestShowApiKeys(ApiKeyProvider.OpenWeatherMap);

    var cut = Render(builder =>
    {
      builder.OpenComponent<CascadingValue<LanguageService>>(0);
      builder.AddAttribute(1, "Value", language);
      builder.AddAttribute(2, "ChildContent", (RenderFragment)(b2 =>
      {
        b2.OpenComponent<ApiKeySettingsModal>(0);
        b2.CloseComponent();
      }));
      builder.CloseComponent();
    });

    cut.WaitForAssertion(() => Assert.Contains("Key 1", cut.Markup));

    // Click Edit, change only the key value, and Save.
    cut.FindAll(".apikey-item__actions button")[1].Click();
    cut.FindAll(".apikey-edit-form input")[1].Change("owm-updated-5678");
    cut.Find(".apikey-edit-form .btn--primary").Click();

    cut.WaitForAssertion(() =>
    {
      Assert.Single(stored.ApiKeys!.OpenWeatherMap!.Entries!);
      Assert.Null(stored.ApiKeys.OpenWeatherMap.Entries![0].Label);
      Assert.Equal("owm-updated-5678", stored.ApiKeys.OpenWeatherMap.Entries[0].Key);
    });
  }
}
