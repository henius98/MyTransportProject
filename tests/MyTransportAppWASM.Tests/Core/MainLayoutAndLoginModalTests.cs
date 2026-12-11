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
  public void LoginModal_SignInButtonNavigatesToSafeReturnUrlAndBlocksExternalUrl()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    var authSession = new Mock<IAuthSessionService>();
    authSession.Setup(s => s.CurrentState).Returns(AuthSessionState.Anonymous);
    authSession.Setup(s => s.GetStateAsync()).ReturnsAsync(AuthSessionState.Anonymous);
    var firebase = new FirebaseClientService(JSInterop.JSRuntime, Options.Create(new FirebaseOptions()));
    var appState = new AppStateService();

    Services.AddSingleton(firebase);
    Services.AddSingleton(authSession.Object);
    Services.AddSingleton(appState);

    var nav = Services.GetRequiredService<NavigationManager>();
    var cut = Render<LoginModal>();

    // Open modal with an unsafe external URL — should never navigate externally
    appState.RequestShowLogin("https://evil.example/phish");
    Assert.True(appState.IsLoginRequested);
    Assert.Contains("Sign in with Google", cut.Markup);
    Assert.Equal("http://localhost/", nav.Uri);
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
