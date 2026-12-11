using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MyTransportAppWASM.Features.Fortune;

namespace MyTransportAppWASM.Tests;

public sealed class FortuneComponentTests : BunitContext
{
  [Fact]
  public void SetupForm_ValidatesRequiredApiKeyAndInvalidBirthDate()
  {
    var baziFlow = new Mock<IBaziFlowService>();
    baziFlow.Setup(s => s.HasApiKeyAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);

    var language = new LanguageService(new HttpClient());
    language.LoadDefaultLanguage();

    Services.AddSingleton(baziFlow.Object);
    Services.AddCascadingValue(_ => language);

    var cut = Render<Fortune>();

    // Submit with empty API key
    cut.Find("form").Submit();
    Assert.Contains("API Key is required", cut.Markup);

    // Fill API key + invalid date
    cut.Find("#bazi-api-key").Change("secret-key");
    cut.Find("#bazi-birth-date").Change("not-a-date");
    cut.Find("form").Submit();
    Assert.Contains("Birth Date must be a valid YYYY-MM-DD date", cut.Markup);

    baziFlow.Verify(
      s => s.SetupProfileAsync(It.IsAny<string>(), It.IsAny<CreateProfileRequest>(), It.IsAny<CancellationToken>()),
      Times.Never);
  }

  [Fact]
  public async Task SetupForm_PreventsDoubleSubmitWhileInFlight()
  {
    var pendingSave = new TaskCompletionSource<bool>();
    var baziFlow = new Mock<IBaziFlowService>();
    baziFlow.Setup(s => s.HasApiKeyAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
    baziFlow.Setup(s => s.SetupProfileAsync(It.IsAny<string>(), It.IsAny<CreateProfileRequest>(), It.IsAny<CancellationToken>()))
      .Returns(pendingSave.Task);

    var language = new LanguageService(new HttpClient());
    language.LoadDefaultLanguage();

    Services.AddSingleton(baziFlow.Object);
    Services.AddCascadingValue(_ => language);

    var cut = Render<Fortune>();
    cut.Find("#bazi-api-key").Change("valid-key");
    cut.Find("#bazi-birth-date").Change("1995-05-15");

    // Trigger two rapid form submissions while first is still awaiting
    var form = cut.Find("form");
    var first = cut.InvokeAsync(() => form.Submit());
    var second = cut.InvokeAsync(() => form.Submit());

    pendingSave.SetResult(false);
    await Task.WhenAll(first, second);

    baziFlow.Verify(
      s => s.SetupProfileAsync("valid-key", It.IsAny<CreateProfileRequest>(), It.IsAny<CancellationToken>()),
      Times.Once);
  }
}
