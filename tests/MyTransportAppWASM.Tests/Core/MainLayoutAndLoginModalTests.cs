using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using MyTransportAppWASM.Core.Layout;

namespace MyTransportAppWASM.Tests;

public sealed class MainLayoutAndLoginModalTests : BunitContext
{
  [Fact]
  public void MainLayout_ErrorBoundary_RecoversWhenRetryClicked()
  {
    var shouldThrow = true;
    RegisterLayoutServices();

    var cut = Render<MainLayout>(parameters => parameters
      .Add(p => p.Body, builder =>
      {
        builder.OpenComponent<ThrowingChild>(0);
        builder.AddAttribute(1, nameof(ThrowingChild.ShouldThrow), shouldThrow);
        builder.CloseComponent();
      }));

    Assert.Contains("alert-danger", cut.Markup);
    var retryButton = cut.Find(".alert-danger button");

    shouldThrow = false;
    retryButton.Click();

    Assert.Contains("Recovered child content", cut.Markup);
    Assert.DoesNotContain("alert-danger", cut.Markup);
  }

  [Fact]
  public async Task LoginModal_SignInButtonNavigatesToSafeReturnUrlAndBlocksExternalUrl()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    var signedInUser = new FirebaseUser { Uid = "u-1", Email = "alice@example.com", DisplayName = "Alice" };
    var authModule = JSInterop.SetupModule("./js/firebase-auth.js");
    authModule.Setup<FirebaseUser?>("signInWithGoogle", _ => true).SetResult(signedInUser);
    var configModule = JSInterop.SetupModule("./js/firebase-config.js");
    configModule.SetupVoid("configureFirebase", _ => true).SetVoidResult();

    var authSession = new Mock<IAuthSessionService>();
    authSession.Setup(s => s.CurrentState).Returns(AuthSessionState.Anonymous);
    authSession.Setup(s => s.GetStateAsync()).ReturnsAsync(AuthSessionState.Anonymous);
    var firebase = new FirebaseClientService(JSInterop.JSRuntime, Options.Create(new FirebaseOptions
    {
      ApiKey = "real-key",
      AuthDomain = "app.firebaseapp.com",
      ProjectId = "app-id",
      AppId = "1:1:web:1"
    }));
    var appState = new AppStateService();

    Services.AddSingleton(firebase);
    Services.AddSingleton(authSession.Object);
    Services.AddSingleton(appState);

    var nav = Services.GetRequiredService<NavigationManager>();
    var cut = Render<LoginModal>();

    // Unsafe external URL must be ignored on sign-in
    appState.RequestShowLogin("https://evil.example/phish");
    await cut.Find("button.auth-btn").ClickAsync(new());
    Assert.Equal("http://localhost/", nav.Uri);

    // Safe relative URL must be navigated to on sign-in
    appState.RequestShowLogin("map");
    await cut.Find("button.auth-btn").ClickAsync(new());
    Assert.EndsWith("/map", nav.Uri);
  }

  private void RegisterLayoutServices()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    var language = new LanguageService(new HttpClient());
    language.LoadDefaultLanguage();

    var storage = new Mock<IBrowserStorageService>();
    var userSettings = new Mock<IUserSettingsService>();
    userSettings.Setup(s => s.GetSettingsAsync()).ReturnsAsync(new UserSettings());
    var authSession = new Mock<IAuthSessionService>();
    authSession.Setup(s => s.CurrentState).Returns(AuthSessionState.Anonymous);
    authSession.Setup(s => s.GetStateAsync()).ReturnsAsync(AuthSessionState.Anonymous);

    Services.AddSingleton(userSettings.Object);
    Services.AddSingleton(new FirebaseClientService(JSInterop.JSRuntime, Options.Create(new FirebaseOptions())));
    Services.AddSingleton(new ThemeService(JSInterop.JSRuntime, userSettings.Object));
    Services.AddSingleton(language);
    Services.AddSingleton(authSession.Object);
    Services.AddSingleton(new AppStateService());
    Services.AddCascadingValue(_ => language);
    Services.AddCascadingValue(_ => AuthSessionState.Anonymous);
  }

  private sealed class ThrowingChild : ComponentBase
  {
    [Parameter] public bool ShouldThrow { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
      if (ShouldThrow)
      {
        throw new InvalidOperationException("Simulated page crash");
      }

      builder.AddMarkupContent(0, "<p>Recovered child content</p>");
    }
  }
}
